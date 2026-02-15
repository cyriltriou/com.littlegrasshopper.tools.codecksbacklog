using System;
using System.Collections.Generic;

namespace CodecksBacklog.Core.Sync
{
    [Serializable]
    public sealed class SyncDiffResult
    {
        public List<BacklogItemRecord> toCreate = new List<BacklogItemRecord>();
        public List<BacklogItemRecord> toUpdate = new List<BacklogItemRecord>();
        public List<SyncConflict> conflicts = new List<SyncConflict>();
    }
}
