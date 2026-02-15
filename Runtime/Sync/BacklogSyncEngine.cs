using System;
using System.Collections.Generic;

namespace CodecksBacklog.Core.Sync
{
    public sealed class BacklogSyncEngine
    {
        public IReadOnlyList<BacklogItemRecord> MergeImportedSeeds(
            IReadOnlyList<BacklogItemRecord> existing,
            IReadOnlyList<BacklogItemSeed> imported)
        {
            var map = new Dictionary<string, BacklogItemRecord>(StringComparer.OrdinalIgnoreCase);
            if (existing != null)
            {
                for (var i = 0; i < existing.Count; i++)
                {
                    var item = existing[i];
                    if (item == null || string.IsNullOrWhiteSpace(item.externalKey))
                        continue;

                    map[item.externalKey] = Clone(item);
                }
            }

            if (imported != null)
            {
                for (var i = 0; i < imported.Count; i++)
                {
                    var seed = imported[i];
                    if (seed == null || string.IsNullOrWhiteSpace(seed.externalKey))
                        continue;

                    if (map.TryGetValue(seed.externalKey, out var existingItem))
                    {
                        var remoteLinked = !string.IsNullOrWhiteSpace(existingItem.cardId);
                        var title = seed.title ?? string.Empty;
                        var body = seed.body ?? string.Empty;

                        var titleChanged = !string.Equals(existingItem.title, title, StringComparison.Ordinal);
                        if (titleChanged)
                            existingItem.title = title;

                        var shouldApplyBody = !remoteLinked || !string.IsNullOrWhiteSpace(body);
                        var bodyChanged = shouldApplyBody && !string.Equals(existingItem.body, body, StringComparison.Ordinal);
                        if (bodyChanged)
                            existingItem.body = body;

                        var sourceChanged = !string.Equals(existingItem.source, seed.source, StringComparison.Ordinal);
                        if (sourceChanged)
                            existingItem.source = seed.source;

                        var statusChanged = existingItem.localStatus != seed.initialStatus;
                        if (statusChanged)
                            existingItem.localStatus = seed.initialStatus;

                        var parent = seed.parentExternalKey ?? string.Empty;
                        var parentChanged = !string.Equals(existingItem.parentExternalKey ?? string.Empty, parent, StringComparison.OrdinalIgnoreCase);
                        if (parentChanged)
                            existingItem.parentExternalKey = parent;

                        var sortIndexChanged = existingItem.sortIndex != seed.sortIndex;
                        if (sortIndexChanged)
                            existingItem.sortIndex = seed.sortIndex;

                        if (remoteLinked && (titleChanged || bodyChanged || statusChanged || parentChanged))
                            existingItem.isDirty = true;

                        if (titleChanged || bodyChanged || sourceChanged || statusChanged || parentChanged || sortIndexChanged)
                            existingItem.updatedAtUtc = DateTime.UtcNow.ToString("O");
                    }
                    else
                    {
                        map[seed.externalKey] = new BacklogItemRecord
                        {
                            externalKey = seed.externalKey,
                            parentExternalKey = seed.parentExternalKey ?? string.Empty,
                            title = seed.title,
                            body = seed.body,
                            source = seed.source,
                            localStatus = seed.initialStatus,
                            remoteStatus = BacklogStatus.Unknown,
                            cardId = string.Empty,
                            cardUrl = string.Empty,
                            isDirty = false,
                            updatedAtUtc = DateTime.UtcNow.ToString("O"),
                            sortIndex = seed.sortIndex
                        };
                    }
                }
            }

            return SortForCache(map.Values);
        }

        public (IReadOnlyList<BacklogItemRecord> items, IReadOnlyList<SyncConflict> conflicts) MergeRemoteSnapshots(
            IReadOnlyList<BacklogItemRecord> existing,
            IReadOnlyList<RemoteBacklogItemSnapshot> incoming)
        {
            var map = new Dictionary<string, BacklogItemRecord>(StringComparer.OrdinalIgnoreCase);
            var conflicts = new List<SyncConflict>();
            var maxSortIndex = 0;

            if (existing != null)
            {
                for (var i = 0; i < existing.Count; i++)
                {
                    var item = existing[i];
                    if (item == null || string.IsNullOrWhiteSpace(item.externalKey))
                        continue;

                    map[item.externalKey] = Clone(item);
                    if (item.sortIndex > maxSortIndex)
                        maxSortIndex = item.sortIndex;
                }
            }

            if (incoming != null)
            {
                for (var i = 0; i < incoming.Count; i++)
                {
                    var remote = incoming[i];
                    if (remote == null || string.IsNullOrWhiteSpace(remote.externalKey))
                        continue;

                    if (!map.TryGetValue(remote.externalKey, out var current))
                    {
                        map[remote.externalKey] = new BacklogItemRecord
                        {
                            externalKey = remote.externalKey,
                            parentExternalKey = remote.parentExternalKey ?? string.Empty,
                            title = string.IsNullOrWhiteSpace(remote.title) ? "Remote card" : remote.title,
                            body = remote.body ?? string.Empty,
                            source = "Codecks",
                            localStatus = remote.status,
                            remoteStatus = remote.status,
                            cardId = remote.cardId,
                            cardUrl = remote.cardUrl,
                            isDirty = false,
                            updatedAtUtc = DateTime.UtcNow.ToString("O"),
                            sortIndex = ++maxSortIndex
                        };
                        continue;
                    }

                    var hadKnownRemote = current.remoteStatus != BacklogStatus.Unknown;
                    var remoteChanged = hadKnownRemote && current.remoteStatus != remote.status;
                    var isConflict = current.isDirty && remoteChanged;

                    if (isConflict)
                    {
                        conflicts.Add(new SyncConflict
                        {
                            externalKey = current.externalKey,
                            localStatus = current.localStatus,
                            cachedRemoteStatus = current.remoteStatus,
                            incomingRemoteStatus = remote.status,
                            reason = "Local item has unsynced changes and remote status changed."
                        });
                    }
                    else if (!current.isDirty)
                    {
                        current.localStatus = remote.status;
                    }

                    current.remoteStatus = remote.status;
                    current.cardId = remote.cardId;
                    current.cardUrl = remote.cardUrl;

                    if (!current.isDirty)
                    {
                        current.parentExternalKey = remote.parentExternalKey ?? string.Empty;

                        if (!string.IsNullOrWhiteSpace(remote.title))
                            current.title = remote.title;

                        if (!string.IsNullOrWhiteSpace(remote.body))
                            current.body = remote.body;
                    }

                    current.updatedAtUtc = DateTime.UtcNow.ToString("O");
                }
            }

            return (SortForCache(map.Values), conflicts);
        }

        public SyncDiffResult ComputePushDiff(
            IReadOnlyList<BacklogItemRecord> localItems,
            IReadOnlyList<RemoteBacklogItemSnapshot> remoteItems)
        {
            var result = new SyncDiffResult();
            var remoteByKey = new Dictionary<string, RemoteBacklogItemSnapshot>(StringComparer.OrdinalIgnoreCase);

            if (remoteItems != null)
            {
                for (var i = 0; i < remoteItems.Count; i++)
                {
                    var remote = remoteItems[i];
                    if (remote == null || string.IsNullOrWhiteSpace(remote.externalKey))
                        continue;
                    remoteByKey[remote.externalKey] = remote;
                }
            }

            if (localItems == null)
                return result;

            for (var i = 0; i < localItems.Count; i++)
            {
                var local = localItems[i];
                if (local == null || string.IsNullOrWhiteSpace(local.externalKey))
                    continue;

                if (!remoteByKey.TryGetValue(local.externalKey, out var remote))
                {
                    result.toCreate.Add(Clone(local));
                    continue;
                }

                var remoteChangedSinceLastPull =
                    local.isDirty &&
                    local.remoteStatus != BacklogStatus.Unknown &&
                    local.remoteStatus != remote.status;

                var localChangedStatusSinceLastPull =
                    local.remoteStatus != BacklogStatus.Unknown &&
                    local.localStatus != local.remoteStatus;

                if (remoteChangedSinceLastPull && localChangedStatusSinceLastPull)
                {
                    result.conflicts.Add(new SyncConflict
                    {
                        externalKey = local.externalKey,
                        localStatus = local.localStatus,
                        cachedRemoteStatus = local.remoteStatus,
                        incomingRemoteStatus = remote.status,
                        reason = "Remote changed since last pull."
                    });
                    continue;
                }

                // Push only local changes. Remote-only changes should be handled via Pull.
                if (local.isDirty)
                    result.toUpdate.Add(Clone(local));
            }

            return result;
        }

        private static BacklogItemRecord Clone(BacklogItemRecord source)
        {
            return new BacklogItemRecord
            {
                externalKey = source.externalKey,
                parentExternalKey = source.parentExternalKey,
                title = source.title,
                body = source.body,
                source = source.source,
                localStatus = source.localStatus,
                remoteStatus = source.remoteStatus,
                cardId = source.cardId,
                cardUrl = source.cardUrl,
                isDirty = source.isDirty,
                updatedAtUtc = source.updatedAtUtc,
                sortIndex = source.sortIndex
            };
        }

        private static IReadOnlyList<BacklogItemRecord> SortForCache(IEnumerable<BacklogItemRecord> items)
        {
            var list = new List<BacklogItemRecord>(items);

            var hasSortIndex = false;
            for (var i = 0; i < list.Count; i++)
            {
                var item = list[i];
                if (item != null && item.sortIndex > 0)
                {
                    hasSortIndex = true;
                    break;
                }
            }

            if (hasSortIndex)
            {
                list.Sort(CompareBySortIndexThenKey);
                return list;
            }

            list.Sort(CompareByKey);
            return list;
        }

        private static int CompareBySortIndexThenKey(BacklogItemRecord left, BacklogItemRecord right)
        {
            if (ReferenceEquals(left, right))
                return 0;
            if (left == null)
                return 1;
            if (right == null)
                return -1;

            var leftHas = left.sortIndex > 0;
            var rightHas = right.sortIndex > 0;
            if (leftHas && rightHas)
            {
                var index = left.sortIndex.CompareTo(right.sortIndex);
                if (index != 0)
                    return index;
            }
            else if (leftHas)
            {
                return -1;
            }
            else if (rightHas)
            {
                return 1;
            }

            return CompareByKey(left, right);
        }

        private static int CompareByKey(BacklogItemRecord left, BacklogItemRecord right)
        {
            if (ReferenceEquals(left, right))
                return 0;
            if (left == null)
                return 1;
            if (right == null)
                return -1;

            return string.Compare(left.externalKey, right.externalKey, StringComparison.OrdinalIgnoreCase);
        }
    }
}
