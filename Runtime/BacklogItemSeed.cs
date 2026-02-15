using System;

namespace CodecksBacklog.Core
{
    [Serializable]
    public sealed class BacklogItemSeed
    {
        public string externalKey = string.Empty;
        public string parentExternalKey = string.Empty;
        public string title = string.Empty;
        public string body = string.Empty;
        public string source = "ActionPlan";
        public string sourceStatusText = string.Empty;
        public BacklogStatus initialStatus = BacklogStatus.NotStarted;
        // Order of appearance in the source file (Backlog.md). 0 means "unknown/unset".
        public int sortIndex;
    }
}
