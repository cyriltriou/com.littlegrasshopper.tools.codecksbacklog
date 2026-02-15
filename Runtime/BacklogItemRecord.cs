using System;

namespace CodecksBacklog.Core
{
    [Serializable]
    public sealed class BacklogItemRecord
    {
        public string externalKey = string.Empty;
        public string parentExternalKey = string.Empty;
        public string title = string.Empty;
        public string body = string.Empty;
        public string source = "ActionPlan";
        public BacklogStatus localStatus = BacklogStatus.NotStarted;
        public BacklogStatus remoteStatus = BacklogStatus.Unknown;
        public string cardId = string.Empty;
        public string cardUrl = string.Empty;
        public bool isDirty;
        public string updatedAtUtc = string.Empty;
        // Order of appearance in Backlog.md. Used only for local file writing and display.
        public int sortIndex;
    }
}
