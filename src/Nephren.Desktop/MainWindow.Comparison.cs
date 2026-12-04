using Nephren.Core;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private CastleDocument? comparisonDocument;
    private string? comparisonBaselineKey;
    private void UpdateCastleComparisonBaseline()
    {
        string? key = null;
        string? workingPath = null;
        if (castle is not null)
        {
            if (workspace is not null && activeCastleFile is Guid id)
            {
                var saved = workspace.Baseline.FirstOrDefault(file => file.Id == id);
                var companion = saved is null ? null : workspace.Baseline.FirstOrDefault(file => file.Path == CastleDocument.CompanionPath(saved.Path));
                var current = workspace.Snapshot.Files.FirstOrDefault(file => file.Id == id);
                if (current is not null) { workingPath = workspace.Resolve(current.Path); key = $"{workspace.Id}:{id}:{saved?.Hash}:{companion?.Hash}"; }
            }
            else key = castle.FilePath is null ? null : $"{castle.FilePath}:{castle.SaveVersion}";
        }
        if (ReferenceEquals(comparisonDocument, castle) && comparisonBaselineKey == key) return;
        comparisonDocument = castle; comparisonBaselineKey = key;
        CastleComparisonSnapshot? baseline = null;
        try
        {
            if (castle is not null && key is not null)
                baseline = workspace is not null && workingPath is not null ? workspace.SavedCastleComparison(workingPath) : castle.CaptureSavedComparison();
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or System.Text.Json.JsonException)
        { comparisonBaselineKey = null; DiagnosticLog.Error("读取蓝图对照基线", error); CastlePane.SetComparisonError(error.Message); return; }
        CastlePane.SetComparisonBaseline(baseline);
    }
}
