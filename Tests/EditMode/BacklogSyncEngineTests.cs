using System.Collections.Generic;
using CodecksBacklog.Core;
using CodecksBacklog.Core.Sync;
using NUnit.Framework;

namespace CodecksBacklog.Tests
{
    public sealed class BacklogSyncEngineTests
    {
        [Test]
        public void ComputePushDiff_ClassifiesCreateUpdateAndConflict()
        {
            var engine = new BacklogSyncEngine();
            var local = new List<BacklogItemRecord>
            {
                new BacklogItemRecord
                {
                    externalKey = "k:create",
                    title = "Create",
                    localStatus = BacklogStatus.NotStarted,
                    remoteStatus = BacklogStatus.Unknown
                },
                new BacklogItemRecord
                {
                    externalKey = "k:update",
                    title = "Update",
                    localStatus = BacklogStatus.Done,
                    remoteStatus = BacklogStatus.InProgress,
                    isDirty = true
                },
                new BacklogItemRecord
                {
                    externalKey = "k:conflict",
                    title = "Conflict",
                    localStatus = BacklogStatus.InProgress,
                    remoteStatus = BacklogStatus.NotStarted,
                    isDirty = true
                }
            };

            var remote = new List<RemoteBacklogItemSnapshot>
            {
                new RemoteBacklogItemSnapshot
                {
                    externalKey = "k:update",
                    status = BacklogStatus.InProgress
                },
                new RemoteBacklogItemSnapshot
                {
                    externalKey = "k:conflict",
                    status = BacklogStatus.Done
                }
            };

            var diff = engine.ComputePushDiff(local, remote);

            Assert.That(diff.toCreate, Has.Count.EqualTo(1));
            Assert.That(diff.toCreate[0].externalKey, Is.EqualTo("k:create"));
            Assert.That(diff.toUpdate, Has.Count.EqualTo(1));
            Assert.That(diff.toUpdate[0].externalKey, Is.EqualTo("k:update"));
            Assert.That(diff.conflicts, Has.Count.EqualTo(1));
            Assert.That(diff.conflicts[0].externalKey, Is.EqualTo("k:conflict"));
        }

        [Test]
        public void MergeRemoteSnapshots_WhenItemNotDirty_UpdatesLocalStatusFromRemote()
        {
            var engine = new BacklogSyncEngine();
            var local = new List<BacklogItemRecord>
            {
                new BacklogItemRecord
                {
                    externalKey = "k:1",
                    title = "Task",
                    localStatus = BacklogStatus.NotStarted,
                    remoteStatus = BacklogStatus.NotStarted,
                    isDirty = false
                }
            };
            var incoming = new List<RemoteBacklogItemSnapshot>
            {
                new RemoteBacklogItemSnapshot
                {
                    externalKey = "k:1",
                    status = BacklogStatus.Done,
                    cardId = "abc"
                }
            };

            var result = engine.MergeRemoteSnapshots(local, incoming);

            Assert.That(result.conflicts, Is.Empty);
            Assert.That(result.items, Has.Count.EqualTo(1));
            Assert.That(result.items[0].localStatus, Is.EqualTo(BacklogStatus.Done));
            Assert.That(result.items[0].remoteStatus, Is.EqualTo(BacklogStatus.Done));
            Assert.That(result.items[0].cardId, Is.EqualTo("abc"));
        }

        [Test]
        public void MergeImportedSeeds_WhenParentChangedAndRemoteLinked_MarksDirtyAndKeepsSortIndex()
        {
            var engine = new BacklogSyncEngine();
            var local = new List<BacklogItemRecord>
            {
                new BacklogItemRecord
                {
                    externalKey = "k:child",
                    title = "Child",
                    parentExternalKey = string.Empty,
                    cardId = "abc",
                    localStatus = BacklogStatus.NotStarted,
                    remoteStatus = BacklogStatus.NotStarted,
                    isDirty = false,
                    sortIndex = 0
                }
            };
            var imported = new List<BacklogItemSeed>
            {
                new BacklogItemSeed
                {
                    externalKey = "k:child",
                    title = "Child",
                    parentExternalKey = "k:parent",
                    initialStatus = BacklogStatus.NotStarted,
                    source = "Backlog",
                    sortIndex = 10
                }
            };

            var merged = engine.MergeImportedSeeds(local, imported);

            Assert.That(merged, Has.Count.EqualTo(1));
            Assert.That(merged[0].parentExternalKey, Is.EqualTo("k:parent"));
            Assert.That(merged[0].isDirty, Is.True);
            Assert.That(merged[0].sortIndex, Is.EqualTo(10));
        }

        [Test]
        public void MergeRemoteSnapshots_WhenItemNotDirty_UpdatesParentFromRemote()
        {
            var engine = new BacklogSyncEngine();
            var local = new List<BacklogItemRecord>
            {
                new BacklogItemRecord
                {
                    externalKey = "k:child",
                    title = "Child",
                    parentExternalKey = string.Empty,
                    localStatus = BacklogStatus.NotStarted,
                    remoteStatus = BacklogStatus.NotStarted,
                    isDirty = false
                }
            };
            var incoming = new List<RemoteBacklogItemSnapshot>
            {
                new RemoteBacklogItemSnapshot
                {
                    externalKey = "k:child",
                    parentExternalKey = "k:parent",
                    status = BacklogStatus.NotStarted,
                    cardId = "abc"
                }
            };

            var result = engine.MergeRemoteSnapshots(local, incoming);

            Assert.That(result.conflicts, Is.Empty);
            Assert.That(result.items[0].parentExternalKey, Is.EqualTo("k:parent"));
        }
    }
}
