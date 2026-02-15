using System;

namespace CodecksBacklog.Core.Sync
{
    [Serializable]
    public sealed class RemoteBacklogItemSnapshot
    {
        public string externalKey = string.Empty;
        public string parentExternalKey = string.Empty;
        public BacklogStatus status = BacklogStatus.Unknown;
        public string cardId = string.Empty;
        public string cardUrl = string.Empty;
        public string rawStatus = string.Empty;
        public string title = string.Empty;
        public string body = string.Empty;
        public string content = string.Empty;
        public bool hasBacklogKey;
    }
}
