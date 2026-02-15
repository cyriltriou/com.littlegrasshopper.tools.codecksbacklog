using System.Collections.Generic;
using CodecksBacklog.Core;
using CodecksBacklog.Editor.Cache;
using CodecksBacklog.Editor.Services;
using NUnit.Framework;
using UnityEngine;

namespace CodecksBacklog.Tests
{
    public sealed class CodecksBacklogSyncServiceAutoPushTests
    {
        [Test]
        public void CountPendingLinkedStatusChanges_CountsOnlyLinkedDirtyStatusDiff()
        {
            var service = new CodecksBacklogSyncService();
            var cache = ScriptableObject.CreateInstance<CodecksBacklogCacheSO>();
            try
            {
                cache.items = new List<BacklogItemRecord>
                {
                    new BacklogItemRecord
                    {
                        externalKey = "k:counted",
                        cardId = "card-1",
                        isDirty = true,
                        localStatus = BacklogStatus.InProgress,
                        remoteStatus = BacklogStatus.NotStarted
                    },
                    new BacklogItemRecord
                    {
                        externalKey = "k:not-dirty",
                        cardId = "card-2",
                        isDirty = false,
                        localStatus = BacklogStatus.InProgress,
                        remoteStatus = BacklogStatus.NotStarted
                    },
                    new BacklogItemRecord
                    {
                        externalKey = "k:same-status",
                        cardId = "card-3",
                        isDirty = true,
                        localStatus = BacklogStatus.Done,
                        remoteStatus = BacklogStatus.Done
                    },
                    new BacklogItemRecord
                    {
                        externalKey = "k:unlinked",
                        cardId = string.Empty,
                        isDirty = true,
                        localStatus = BacklogStatus.InProgress,
                        remoteStatus = BacklogStatus.NotStarted
                    }
                };

                var count = service.CountPendingLinkedStatusChanges(cache);
                Assert.That(count, Is.EqualTo(1));
            }
            finally
            {
                Object.DestroyImmediate(cache);
            }
        }
    }
}
