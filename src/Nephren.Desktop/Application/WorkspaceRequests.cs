using Nephren.Core;

namespace Nephren.Desktop;

internal sealed record LordCreationRequest(string Name,string DataDirectory,LordDocument Behavior,CastleDocument Castle,byte[]? Avatar);
internal sealed record RecoveryRequest(string Kind,string Name,bool ContinueOriginal=false,WorkspaceRecoveryEntry? Entry=null,
    string? BackupPath=null,WorkspaceBackupInfo? Backup=null,WorkspaceHistoryEntry? History=null,ArchivedCustomLord? Deleted=null,ArchivedWorkspaceFile? File=null);
