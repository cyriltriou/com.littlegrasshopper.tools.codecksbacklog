using System;

namespace CodecksBacklog.Core.Sync
{
    [Serializable]
    public sealed class SyncConflict
    {
        public string externalKey = string.Empty;
        public BacklogStatus localStatus = BacklogStatus.Unknown;
        public BacklogStatus cachedRemoteStatus = BacklogStatus.Unknown;
        public BacklogStatus incomingRemoteStatus = BacklogStatus.Unknown;
        public string reason = string.Empty;
    }
}
