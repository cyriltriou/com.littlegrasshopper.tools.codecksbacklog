using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CodecksBacklog.Core;
using CodecksBacklog.Editor.Adapters;
using CodecksBacklog.Editor.Cache;
using CodecksBacklog.Editor.Config;
using CodecksBacklog.Editor.Services;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CodecksBacklog.Editor.UI
{
    public sealed class CodecksBacklogEditorWindow : EditorWindow
    {
        private enum StatusFilter
        {
            Any = 0,
            NotStarted = 1,
            InProgress = 2,
            Standby = 3,
            Done = 4,
            Unknown = 5
        }

        private enum SortMode
        {
            ExternalKey = 0,
            Title = 1,
            LocalStatus = 2,
            RemoteStatus = 3,
            CardId = 4,
            UpdatedAt = 5,
            FileOrder = 6
        }

        private readonly CodecksBacklogSyncService syncService = new CodecksBacklogSyncService();
        private readonly EditorPrefsTokenStore tokenStore = new EditorPrefsTokenStore();

        private CodecksBacklogConfigSO config;
        private CodecksBacklogCacheSO cache;
        private readonly List<BacklogItemRecord> viewItems = new List<BacklogItemRecord>();
        private readonly Dictionary<string, BacklogItemRecord> cacheIndexByKey = new Dictionary<string, BacklogItemRecord>(StringComparer.OrdinalIgnoreCase);

        private ObjectField configField;
        private Toggle includeUntrackedToggle;
        private Toggle autoPushStatusToggle;
        private Toggle autoPushFullSyncToggle;
        private IntegerField autoPushDebounceField;
        private IntegerField autoPushMaxCreateField;
        private TextField tokenField;
        private Button saveTokenButton;
        private Button importButton;
        private Button writeBacklogButton;
        private Button normalizeBacklogButton;
        private Button connectButton;
        private Button pullButton;
        private Button pushButton;
        private ListView itemsListView;
        private Label statusLabel;
        private Label summaryLabel;
        private VisualElement listControlsRow;
        private TextField searchField;
        private EnumField localStatusFilterField;
        private Toggle dirtyOnlyToggle;
        private Toggle linkedOnlyToggle;
        private EnumField sortModeField;
        private Toggle sortDescendingToggle;
        private CancellationTokenSource autoPushCts;
        private bool isBusy;

        private const float TitleColumnWidth = 220f;
        private const float StatusColumnWidth = 140f;
        private const float RemoteColumnWidth = 120f;
        private const float IdColumnWidth = 260f;
        private const float DirtyColumnWidth = 70f;
        private const int DescriptionPreviewMaxChars = 140;
        private const int MinAutoPushDebounceMs = 200;
        private const int MaxAutoPushDebounceMs = 30000;
        private const int MinAutoPushMaxCreate = 1;
        private const int MaxAutoPushMaxCreate = 5000;

        [MenuItem("Tools/Roguelite Survivor/Codecks Backlog/Codecks Backlog System")]
        public static void OpenWindow()
        {
            var window = GetWindow<CodecksBacklogEditorWindow>();
            window.titleContent = new GUIContent("Codecks Backlog");
            window.minSize = new Vector2(900f, 420f);
            window.Show();
        }

        public void CreateGUI()
        {
            EnsureAssetsLoaded();
            BuildUi(rootVisualElement);
            RefreshUi();
        }

        private void OnDisable()
        {
            if (autoPushCts != null)
            {
                autoPushCts.Cancel();
                autoPushCts.Dispose();
                autoPushCts = null;
            }
        }

        private void EnsureAssetsLoaded()
        {
            config = CodecksBacklogAssetUtility.LoadOrCreateConfig();
            cache = CodecksBacklogAssetUtility.LoadOrCreateCache(config);
        }

        private void BuildUi(VisualElement root)
        {
            root.Clear();
            root.style.flexDirection = FlexDirection.Column;
            root.style.paddingLeft = 8f;
            root.style.paddingRight = 8f;
            root.style.paddingTop = 8f;
            root.style.paddingBottom = 8f;

            var title = new Label("Codecks Backlog System");
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.fontSize = 14;
            title.style.marginBottom = 8f;
            root.Add(title);

            configField = new ObjectField("Config")
            {
                objectType = typeof(CodecksBacklogConfigSO),
                value = config
            };
            configField.RegisterValueChangedCallback(OnConfigChanged);
            root.Add(configField);

            includeUntrackedToggle = new Toggle("Include cards without backlog key (listing mode)");
            includeUntrackedToggle.style.marginTop = 6f;
            includeUntrackedToggle.RegisterValueChangedCallback(evt =>
            {
                if (config == null)
                    return;

                config.includeCardsWithoutBacklogKey = evt.newValue;
                CodecksBacklogAssetUtility.SaveAsset(config);
            });
            root.Add(includeUntrackedToggle);

            var automationRow = new VisualElement();
            automationRow.style.flexDirection = FlexDirection.Row;
            automationRow.style.alignItems = Align.Center;
            automationRow.style.marginTop = 4f;
            automationRow.style.marginBottom = 2f;
            root.Add(automationRow);

            autoPushStatusToggle = new Toggle("Auto push status on change");
            autoPushStatusToggle.RegisterValueChangedCallback(evt =>
            {
                if (config == null)
                    return;

                config.autoPushStatusOnChange = evt.newValue;
                CodecksBacklogAssetUtility.SaveAsset(config);
            });
            automationRow.Add(autoPushStatusToggle);

            autoPushFullSyncToggle = new Toggle("Auto sync backlog on change (create/update)");
            autoPushFullSyncToggle.style.marginLeft = 10f;
            autoPushFullSyncToggle.RegisterValueChangedCallback(evt =>
            {
                if (config == null)
                    return;

                config.autoPushFullSyncOnChange = evt.newValue;
                CodecksBacklogAssetUtility.SaveAsset(config);
            });
            automationRow.Add(autoPushFullSyncToggle);

            autoPushMaxCreateField = new IntegerField("Max creates/run");
            autoPushMaxCreateField.style.width = 210f;
            autoPushMaxCreateField.style.marginLeft = 8f;
            autoPushMaxCreateField.RegisterValueChangedCallback(evt =>
            {
                if (config == null)
                    return;

                config.autoPushMaxCreatePerRun = Mathf.Clamp(evt.newValue, MinAutoPushMaxCreate, MaxAutoPushMaxCreate);
                autoPushMaxCreateField.SetValueWithoutNotify(config.autoPushMaxCreatePerRun);
                CodecksBacklogAssetUtility.SaveAsset(config);
            });
            automationRow.Add(autoPushMaxCreateField);

            autoPushDebounceField = new IntegerField("Debounce (ms)");
            autoPushDebounceField.style.width = 220f;
            autoPushDebounceField.style.marginLeft = 8f;
            autoPushDebounceField.RegisterValueChangedCallback(evt =>
            {
                if (config == null)
                    return;

                config.autoPushDebounceMs = Mathf.Clamp(evt.newValue, MinAutoPushDebounceMs, MaxAutoPushDebounceMs);
                autoPushDebounceField.SetValueWithoutNotify(config.autoPushDebounceMs);
                CodecksBacklogAssetUtility.SaveAsset(config);
            });
            automationRow.Add(autoPushDebounceField);

            var tokenRow = new VisualElement();
            tokenRow.style.flexDirection = FlexDirection.Row;
            tokenRow.style.marginTop = 6f;
            tokenRow.style.marginBottom = 6f;
            root.Add(tokenRow);

            tokenField = new TextField("Codecks API token");
            tokenField.isPasswordField = true;
            tokenField.style.flexGrow = 1f;
            tokenRow.Add(tokenField);

            saveTokenButton = new Button(SaveToken) { text = "Save token" };
            saveTokenButton.style.marginLeft = 8f;
            tokenRow.Add(saveTokenButton);

            var actionsRow = new VisualElement();
            actionsRow.style.flexDirection = FlexDirection.Row;
            actionsRow.style.marginTop = 2f;
            actionsRow.style.marginBottom = 6f;
            root.Add(actionsRow);

            importButton = new Button(() => RunAsync("Import Backlog", ImportActionPlanAsync))
            {
                text = "Import Backlog"
            };
            actionsRow.Add(importButton);

            writeBacklogButton = new Button(() => RunAsync("Write Backlog", WriteBacklogAsync))
            {
                text = "Write Backlog"
            };
            writeBacklogButton.style.marginLeft = 6f;
            actionsRow.Add(writeBacklogButton);

            normalizeBacklogButton = new Button(() => RunAsync("Normalize Backlog", NormalizeBacklogAsync))
            {
                text = "Normalize Backlog"
            };
            normalizeBacklogButton.style.marginLeft = 6f;
            actionsRow.Add(normalizeBacklogButton);

            connectButton = new Button(() => RunAsync("Connect", ConnectAsync))
            {
                text = "Connect"
            };
            connectButton.style.marginLeft = 6f;
            actionsRow.Add(connectButton);

            pullButton = new Button(() => RunAsync("Pull", PullAsync))
            {
                text = "Pull"
            };
            pullButton.style.marginLeft = 6f;
            actionsRow.Add(pullButton);

            pushButton = new Button(() => RunAsync("Push", PushAsync))
            {
                text = "Push"
            };
            pushButton.style.marginLeft = 6f;
            actionsRow.Add(pushButton);

            summaryLabel = new Label();
            summaryLabel.style.marginBottom = 6f;
            root.Add(summaryLabel);

            statusLabel = new Label();
            statusLabel.style.marginBottom = 8f;
            root.Add(statusLabel);

            listControlsRow = BuildListControlsRow();
            root.Add(listControlsRow);
            root.Add(BuildListHeaderRow());

            itemsListView = new ListView
            {
                showBorder = true,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly,
                virtualizationMethod = CollectionVirtualizationMethod.DynamicHeight,
                makeItem = MakeRow,
                bindItem = BindRow
            };
            itemsListView.itemsSource = viewItems;
            itemsListView.style.flexGrow = 1f;
            root.Add(itemsListView);
        }

        private VisualElement MakeRow()
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.FlexStart;
            row.style.paddingTop = 2f;
            row.style.paddingBottom = 2f;

            var title = new Label();
            title.name = "title";
            title.style.width = TitleColumnWidth;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.unityTextAlign = TextAnchor.UpperLeft;
            title.style.whiteSpace = WhiteSpace.Normal;
            title.style.overflow = Overflow.Hidden;
            row.Add(title);

            var description = new Label();
            description.name = "description";
            description.style.flexGrow = 1f;
            description.style.marginLeft = 6f;
            description.style.fontSize = 11;
            description.style.unityTextAlign = TextAnchor.UpperLeft;
            description.style.whiteSpace = WhiteSpace.Normal;
            description.style.overflow = Overflow.Hidden;
            row.Add(description);

            var status = new EnumField(BacklogStatus.NotStarted);
            status.name = "localStatus";
            status.style.width = StatusColumnWidth;
            status.RegisterValueChangedCallback(evt =>
            {
                if (!(status.userData is BacklogItemRecord item))
                    return;
                if (cache == null)
                    return;
                if (!(evt.newValue is BacklogStatus newStatus))
                    return;

                syncService.SetLocalStatus(cache, item, newStatus);
                RebuildView();
                RefreshSummary();
                ScheduleAutoPushIfNeeded("Local status changed");
            });
            row.Add(status);

            var remote = new Label();
            remote.name = "remoteStatus";
            remote.style.width = RemoteColumnWidth;
            remote.style.unityTextAlign = TextAnchor.MiddleCenter;
            row.Add(remote);

            var card = new Label();
            card.name = "cardId";
            card.style.width = IdColumnWidth;
            card.style.unityTextAlign = TextAnchor.MiddleLeft;
            row.Add(card);

            var dirty = new Label();
            dirty.name = "dirty";
            dirty.style.width = DirtyColumnWidth;
            dirty.style.unityTextAlign = TextAnchor.MiddleCenter;
            row.Add(dirty);

            return row;
        }

        private void BindRow(VisualElement element, int index)
        {
            if (element == null || index < 0 || index >= viewItems.Count)
                return;

            var item = viewItems[index];

            var title = element.Q<Label>("title");
            if (title != null)
            {
                title.text = item != null ? (item.title ?? string.Empty) : "<null>";
                title.tooltip = item != null ? (item.externalKey ?? string.Empty) : string.Empty;
                title.style.paddingLeft = ComputeDepth(item) * 12f;
            }

            var description = element.Q<Label>("description");
            if (description != null)
            {
                description.text = item != null ? Preview(item.body, DescriptionPreviewMaxChars) : "-";
                description.tooltip = item != null ? (item.body ?? string.Empty) : string.Empty;
            }

            var status = element.Q<EnumField>("localStatus");
            if (status != null)
            {
                status.userData = item;
                status.SetValueWithoutNotify(item != null ? item.localStatus : BacklogStatus.Unknown);
            }

            var remote = element.Q<Label>("remoteStatus");
            if (remote != null)
                remote.text = item != null ? item.remoteStatus.ToString() : "-";

            var card = element.Q<Label>("cardId");
            if (card != null)
                card.text = item != null && !string.IsNullOrWhiteSpace(item.cardId) ? item.cardId : "-";

            var dirty = element.Q<Label>("dirty");
            if (dirty != null)
                dirty.text = item != null && item.isDirty ? "Dirty" : "Clean";
        }

        private void OnConfigChanged(ChangeEvent<UnityEngine.Object> evt)
        {
            config = evt.newValue as CodecksBacklogConfigSO;
            if (config == null)
            {
                config = CodecksBacklogAssetUtility.LoadOrCreateConfig();
                configField.SetValueWithoutNotify(config);
            }

            cache = CodecksBacklogAssetUtility.LoadOrCreateCache(config);
            RefreshUi();
        }

        private void SaveToken()
        {
            if (config == null || tokenField == null)
                return;

            tokenStore.SaveToken(config.tokenEditorPrefsKey, tokenField.value);
            SetStatus("Token saved in EditorPrefs.");
        }

        private async Task ImportActionPlanAsync(CancellationToken cancellationToken)
        {
            await Task.Yield();
            var count = syncService.ImportFromActionPlan(config, cache);
            SetStatus(string.Format(
                "Import done. {0} items in cache. Source: {1}",
                count,
                config != null ? config.actionPlanPath : "<null>"));
            RefreshUi();
            ScheduleAutoPushIfNeeded("Import Backlog");
        }

        private async Task WriteBacklogAsync(CancellationToken cancellationToken)
        {
            await Task.Yield();

            var count = syncService.WriteBacklogFile(config, cache);
            SetStatus(string.Format(
                "Write done. {0} items exported. Target: {1}",
                count,
                config != null ? config.actionPlanPath : "<null>"));

            var path = config != null ? (config.actionPlanPath ?? string.Empty) : string.Empty;
            path = path.Replace('\\', '/');
            if (path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                AssetDatabase.Refresh();

            RefreshUi();
        }

        private async Task NormalizeBacklogAsync(CancellationToken cancellationToken)
        {
            await Task.Yield();
            var count = syncService.NormalizeBacklogFile(config);
            SetStatus(string.Format(
                "Normalize done. {0} checkbox task(s) found in {1}.",
                count,
                config != null ? config.actionPlanPath : "<null>"));

            var path = config != null ? (config.actionPlanPath ?? string.Empty) : string.Empty;
            path = path.Replace('\\', '/');
            if (path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                AssetDatabase.Refresh();

            RefreshUi();
        }

        private async Task ConnectAsync(CancellationToken cancellationToken)
        {
            var token = GetTokenOrThrow();
            var summary = await syncService.ConnectAsync(config, token, cancellationToken);
            SetStatus(string.Format(
                "Connected to account '{0}'. Project: {1}. Cards (deck scope): {2} | With backlog key: {3} | Included: {4}. Decks: {5}. Deck target: {6}.",
                summary.accountName,
                string.IsNullOrWhiteSpace(summary.projectName) ? "<all>" : summary.projectName,
                summary.cardsInScope,
                summary.cardsWithBacklogKey,
                summary.cardsIncluded,
                summary.decks,
                string.IsNullOrWhiteSpace(summary.resolvedDeckId) ? "<none>" : summary.resolvedDeckId));
        }

        private async Task PullAsync(CancellationToken cancellationToken)
        {
            var token = GetTokenOrThrow();
            var summary = await syncService.PullAsync(config, cache, token, cancellationToken);
            SetStatus(string.Format(
                "Pull done. Remote: {0}, cache: {1}, conflicts: {2}.",
                summary.remoteItems,
                summary.cacheItems,
                summary.conflicts));
            RefreshUi();
        }

        private async Task PushAsync(CancellationToken cancellationToken)
        {
            var token = GetTokenOrThrow();
            var summary = await syncService.PushAsync(config, cache, token, cancellationToken);
            SetStatus(string.Format(
                "Push done. Created: {0}, updated: {1}, conflicts: {2}.",
                summary.created,
                summary.updated,
                summary.conflicts));
            RefreshUi();
        }

        private async Task PushAsyncWithGuard(CancellationToken cancellationToken, int maxCreatesGuard)
        {
            var token = GetTokenOrThrow();
            var summary = await syncService.PushAsync(config, cache, token, cancellationToken, maxCreatesGuard);
            SetStatus(string.Format(
                "Auto sync done. Created: {0}, updated: {1}, conflicts: {2}.",
                summary.created,
                summary.updated,
                summary.conflicts));
            RefreshUi();
        }

        private string GetTokenOrThrow()
        {
            var token = tokenField != null ? tokenField.value : string.Empty;
            if (string.IsNullOrWhiteSpace(token))
                token = tokenStore.LoadToken(config.tokenEditorPrefsKey);

            if (string.IsNullOrWhiteSpace(token))
                throw new InvalidOperationException("Codecks API token is empty. Fill the field and click Save token.");

            return token.Trim();
        }

        private async void RunAsync(string operationName, Func<CancellationToken, Task> operation)
        {
            if (isBusy)
                return;

            isBusy = true;
            SetControlsEnabled(false);
            SetStatus(operationName + "...");

            try
            {
                await operation(CancellationToken.None);
            }
            catch (Exception exception)
            {
                if (cache != null)
                {
                    cache.lastError = exception.Message;
                    CodecksBacklogAssetUtility.SaveAsset(cache);
                }

                SetStatus("Error: " + exception.Message);
                Debug.LogException(exception);
            }
            finally
            {
                isBusy = false;
                SetControlsEnabled(true);
                RefreshSummary();
                Repaint();
            }
        }

        private void RefreshUi()
        {
            if (config == null)
                return;

            if (tokenField != null)
                tokenField.SetValueWithoutNotify(tokenStore.LoadToken(config.tokenEditorPrefsKey));

            if (includeUntrackedToggle != null)
                includeUntrackedToggle.SetValueWithoutNotify(config.includeCardsWithoutBacklogKey);

            if (autoPushStatusToggle != null)
                autoPushStatusToggle.SetValueWithoutNotify(config.autoPushStatusOnChange);

            if (autoPushFullSyncToggle != null)
                autoPushFullSyncToggle.SetValueWithoutNotify(config.autoPushFullSyncOnChange);

            if (autoPushMaxCreateField != null)
                autoPushMaxCreateField.SetValueWithoutNotify(GetAutoPushMaxCreatePerRun());

            if (autoPushDebounceField != null)
                autoPushDebounceField.SetValueWithoutNotify(GetAutoPushDebounceMs());

            RebuildView();
            RefreshSummary();
        }

        private void RefreshSummary()
        {
            if (summaryLabel == null || cache == null || cache.items == null)
                return;

            var total = cache.items.Count;
            var dirty = 0;
            var linked = 0;
            for (var i = 0; i < viewItems.Count; i++)
            {
                var item = viewItems[i];
                if (item == null)
                    continue;
                if (item.isDirty)
                    dirty++;
                if (!string.IsNullOrWhiteSpace(item.cardId))
                    linked++;
            }

            summaryLabel.text = string.Format(
                "View: {0}/{1} | Linked cards: {2} | Dirty: {3} | Last import: {4} | Last write: {5} | Last pull: {6} | Last push: {7}",
                viewItems.Count,
                total,
                linked,
                dirty,
                Fmt(cache.lastImportUtc),
                Fmt(cache.lastWriteUtc),
                Fmt(cache.lastPullUtc),
                Fmt(cache.lastPushUtc));

            if (!string.IsNullOrWhiteSpace(cache.lastError))
                summaryLabel.text += "\nLast error: " + cache.lastError;
        }

        private void SetControlsEnabled(bool enabled)
        {
            try
            {
                if (configField != null) configField.SetEnabled(enabled);
                if (tokenField != null) tokenField.SetEnabled(enabled);
                if (saveTokenButton != null) saveTokenButton.SetEnabled(enabled);
                if (importButton != null) importButton.SetEnabled(enabled);
                if (writeBacklogButton != null) writeBacklogButton.SetEnabled(enabled);
                if (normalizeBacklogButton != null) normalizeBacklogButton.SetEnabled(enabled);
                if (connectButton != null) connectButton.SetEnabled(enabled);
                if (pullButton != null) pullButton.SetEnabled(enabled);
                if (pushButton != null) pushButton.SetEnabled(enabled);
                if (listControlsRow != null) listControlsRow.SetEnabled(enabled);
                if (itemsListView != null) itemsListView.SetEnabled(enabled);
                if (includeUntrackedToggle != null) includeUntrackedToggle.SetEnabled(enabled);
                if (autoPushStatusToggle != null) autoPushStatusToggle.SetEnabled(enabled);
                if (autoPushFullSyncToggle != null) autoPushFullSyncToggle.SetEnabled(enabled);
                if (autoPushMaxCreateField != null) autoPushMaxCreateField.SetEnabled(enabled);
                if (autoPushDebounceField != null) autoPushDebounceField.SetEnabled(enabled);
            }
            finally
            {
                // Safety net: if any parent element ended up disabled (domain reload/UI rebuild edge cases),
                // restore the root enabled state when we exit the busy state.
                if (enabled && rootVisualElement != null)
                    rootVisualElement.SetEnabled(true);
            }
        }

        private void SetStatus(string message)
        {
            if (statusLabel != null)
                statusLabel.text = message;
        }

        private int GetAutoPushDebounceMs()
        {
            if (config == null)
                return 1200;

            return Mathf.Clamp(config.autoPushDebounceMs, MinAutoPushDebounceMs, MaxAutoPushDebounceMs);
        }

        private int GetAutoPushMaxCreatePerRun()
        {
            if (config == null)
                return 50;

            return Mathf.Clamp(config.autoPushMaxCreatePerRun, MinAutoPushMaxCreate, MaxAutoPushMaxCreate);
        }

        private void ScheduleAutoPushIfNeeded(string reason)
        {
            if (config == null || cache == null)
                return;

            var autoStatus = config.autoPushStatusOnChange;
            var autoFull = config.autoPushFullSyncOnChange;
            if (!autoStatus && !autoFull)
                return;

            var pending = autoFull
                ? syncService.CountPotentialAutoSyncChanges(cache)
                : syncService.CountPendingLinkedStatusChanges(cache);
            if (pending <= 0)
                return;

            if (autoPushCts != null)
            {
                autoPushCts.Cancel();
                autoPushCts.Dispose();
            }

            autoPushCts = new CancellationTokenSource();
            _ = RunAutoPushAfterDebounceAsync(reason, pending, autoPushCts.Token);
        }

        private async Task RunAutoPushAfterDebounceAsync(string reason, int pending, CancellationToken cancellationToken)
        {
            try
            {
                var delayMs = GetAutoPushDebounceMs();
                var unit = config != null && config.autoPushFullSyncOnChange ? "candidate change(s)" : "pending status change(s)";
                SetStatus(string.Format(
                    "Auto Push scheduled in {0} ms ({1} {2}, reason: {3}).",
                    delayMs,
                    pending,
                    unit,
                    reason));
                await Task.Delay(delayMs, cancellationToken);

                while (isBusy)
                    await Task.Delay(100, cancellationToken);

                if (config != null && config.autoPushFullSyncOnChange)
                {
                    var refreshedPotential = syncService.CountPotentialAutoSyncChanges(cache);
                    if (refreshedPotential <= 0)
                        return;

                    var guard = GetAutoPushMaxCreatePerRun();
                    RunAsync(
                        string.Format("Auto Sync Push ({0} candidate change(s), max create {1})", refreshedPotential, guard),
                        ct => PushAsyncWithGuard(ct, guard));
                    return;
                }

                var refreshedPending = syncService.CountPendingLinkedStatusChanges(cache);
                if (refreshedPending <= 0)
                    return;

                RunAsync(
                    string.Format("Auto Push ({0} status change(s))", refreshedPending),
                    PushAsync);
            }
            catch (OperationCanceledException)
            {
                // Debounce cancellation is expected when a new status change arrives.
            }
        }

        private VisualElement BuildListControlsRow()
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.marginBottom = 6f;

            searchField = new TextField("Search");
            searchField.style.flexGrow = 1f;
            searchField.RegisterValueChangedCallback(_ =>
            {
                RebuildView();
                RefreshSummary();
            });
            row.Add(searchField);

            localStatusFilterField = new EnumField("Local", StatusFilter.Any);
            localStatusFilterField.style.marginLeft = 10f;
            localStatusFilterField.style.width = 200f;
            localStatusFilterField.RegisterValueChangedCallback(_ =>
            {
                RebuildView();
                RefreshSummary();
            });
            row.Add(localStatusFilterField);

            dirtyOnlyToggle = new Toggle("Dirty");
            dirtyOnlyToggle.style.marginLeft = 10f;
            dirtyOnlyToggle.RegisterValueChangedCallback(_ =>
            {
                RebuildView();
                RefreshSummary();
            });
            row.Add(dirtyOnlyToggle);

            linkedOnlyToggle = new Toggle("Linked");
            linkedOnlyToggle.style.marginLeft = 6f;
            linkedOnlyToggle.RegisterValueChangedCallback(_ =>
            {
                RebuildView();
                RefreshSummary();
            });
            row.Add(linkedOnlyToggle);

            sortModeField = new EnumField("Sort", SortMode.ExternalKey);
            sortModeField.style.marginLeft = 10f;
            sortModeField.style.width = 180f;
            sortModeField.RegisterValueChangedCallback(_ =>
            {
                RebuildView();
                RefreshSummary();
            });
            row.Add(sortModeField);

            sortDescendingToggle = new Toggle("Desc");
            sortDescendingToggle.style.marginLeft = 6f;
            sortDescendingToggle.RegisterValueChangedCallback(_ =>
            {
                RebuildView();
                RefreshSummary();
            });
            row.Add(sortDescendingToggle);

            var clearButton = new Button(() =>
            {
                if (searchField != null) searchField.SetValueWithoutNotify(string.Empty);
                if (localStatusFilterField != null) localStatusFilterField.SetValueWithoutNotify(StatusFilter.Any);
                if (dirtyOnlyToggle != null) dirtyOnlyToggle.SetValueWithoutNotify(false);
                if (linkedOnlyToggle != null) linkedOnlyToggle.SetValueWithoutNotify(false);
                RebuildView();
                RefreshSummary();
            })
            { text = "Clear" };
            clearButton.style.marginLeft = 10f;
            row.Add(clearButton);

            return row;
        }

        private void RebuildView()
        {
            viewItems.Clear();
            cacheIndexByKey.Clear();

            if (cache == null || cache.items == null)
            {
                if (itemsListView != null)
                    itemsListView.Rebuild();
                return;
            }

            for (var i = 0; i < cache.items.Count; i++)
            {
                var item = cache.items[i];
                if (item == null || string.IsNullOrWhiteSpace(item.externalKey))
                    continue;
                cacheIndexByKey[item.externalKey] = item;
            }

            var query = searchField != null ? (searchField.value ?? string.Empty).Trim() : string.Empty;
            var dirtyOnly = dirtyOnlyToggle != null && dirtyOnlyToggle.value;
            var linkedOnly = linkedOnlyToggle != null && linkedOnlyToggle.value;

            var localFilter = StatusFilter.Any;
            if (localStatusFilterField != null && localStatusFilterField.value is StatusFilter filterValue)
                localFilter = filterValue;

            for (var i = 0; i < cache.items.Count; i++)
            {
                var item = cache.items[i];
                if (item == null)
                    continue;

                if (dirtyOnly && !item.isDirty)
                    continue;

                if (linkedOnly && string.IsNullOrWhiteSpace(item.cardId))
                    continue;

                if (localFilter != StatusFilter.Any && !MatchesLocalStatus(item.localStatus, localFilter))
                    continue;

                if (!MatchesQuery(item, query))
                    continue;

                viewItems.Add(item);
            }

            var sortMode = SortMode.ExternalKey;
            if (sortModeField != null && sortModeField.value is SortMode modeValue)
                sortMode = modeValue;

            var descending = sortDescendingToggle != null && sortDescendingToggle.value;
            viewItems.Sort((left, right) => CompareItems(left, right, sortMode, descending));

            if (itemsListView != null)
                itemsListView.Rebuild();
        }

        private static bool MatchesLocalStatus(BacklogStatus status, StatusFilter filter)
        {
            switch (filter)
            {
                case StatusFilter.NotStarted:
                    return status == BacklogStatus.NotStarted;
                case StatusFilter.InProgress:
                    return status == BacklogStatus.InProgress;
                case StatusFilter.Standby:
                    return status == BacklogStatus.Standby;
                case StatusFilter.Done:
                    return status == BacklogStatus.Done;
                case StatusFilter.Unknown:
                    return status == BacklogStatus.Unknown;
                case StatusFilter.Any:
                default:
                    return true;
            }
        }

        private static bool MatchesQuery(BacklogItemRecord item, string query)
        {
            if (string.IsNullOrWhiteSpace(query))
                return true;

            if (item == null)
                return false;

            return
                Contains(item.title, query) ||
                Contains(item.body, query) ||
                Contains(item.externalKey, query) ||
                Contains(item.cardId, query) ||
                Contains(item.cardUrl, query);
        }

        private static bool Contains(string haystack, string needle)
        {
            return !string.IsNullOrWhiteSpace(haystack) &&
                   haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static int CompareItems(BacklogItemRecord left, BacklogItemRecord right, SortMode mode, bool descending)
        {
            var result = CompareItems(left, right, mode);
            if (descending)
                result = -result;
            return result;
        }

        private static int CompareItems(BacklogItemRecord left, BacklogItemRecord right, SortMode mode)
        {
            if (ReferenceEquals(left, right))
                return 0;
            if (left == null)
                return 1;
            if (right == null)
                return -1;

            int result;
            switch (mode)
            {
                case SortMode.Title:
                    result = CompareText(left.title, right.title);
                    break;
                case SortMode.LocalStatus:
                    result = CompareStatus(left.localStatus, right.localStatus);
                    break;
                case SortMode.RemoteStatus:
                    result = CompareStatus(left.remoteStatus, right.remoteStatus);
                    break;
                case SortMode.CardId:
                    result = CompareText(left.cardId, right.cardId);
                    break;
                case SortMode.UpdatedAt:
                    result = CompareText(left.updatedAtUtc, right.updatedAtUtc);
                    break;
                case SortMode.FileOrder:
                    result = CompareSortIndex(left.sortIndex, right.sortIndex);
                    break;
                case SortMode.ExternalKey:
                default:
                    result = CompareText(left.externalKey, right.externalKey);
                    break;
            }

            if (result != 0)
                return result;

            result = CompareText(left.externalKey, right.externalKey);
            if (result != 0)
                return result;

            return CompareText(left.title, right.title);
        }

        private static int CompareStatus(BacklogStatus left, BacklogStatus right)
        {
            return StatusSortKey(left).CompareTo(StatusSortKey(right));
        }

        private static int CompareSortIndex(int left, int right)
        {
            var leftEmpty = left <= 0;
            var rightEmpty = right <= 0;
            if (leftEmpty && rightEmpty)
                return 0;
            if (leftEmpty)
                return 1;
            if (rightEmpty)
                return -1;

            return left.CompareTo(right);
        }

        private static int StatusSortKey(BacklogStatus status)
        {
            switch (status)
            {
                case BacklogStatus.NotStarted:
                    return 0;
                case BacklogStatus.InProgress:
                    return 1;
                case BacklogStatus.Standby:
                    return 2;
                case BacklogStatus.Done:
                    return 3;
                default:
                    return 4;
            }
        }

        private static int CompareText(string left, string right)
        {
            left = left ?? string.Empty;
            right = right ?? string.Empty;

            var leftEmpty = string.IsNullOrWhiteSpace(left);
            var rightEmpty = string.IsNullOrWhiteSpace(right);
            if (leftEmpty && rightEmpty)
                return 0;
            if (leftEmpty)
                return 1;
            if (rightEmpty)
                return -1;

            return string.Compare(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private static string Fmt(string isoUtc)
        {
            if (string.IsNullOrWhiteSpace(isoUtc))
                return "-";

            if (DateTime.TryParse(isoUtc, out var parsed))
                return parsed.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

            return isoUtc;
        }

        private static VisualElement BuildListHeaderRow()
        {
            var header = new VisualElement();
            header.style.flexDirection = FlexDirection.Row;
            header.style.alignItems = Align.Center;
            header.style.paddingTop = 2f;
            header.style.paddingBottom = 4f;
            header.style.marginBottom = 2f;
            header.style.borderBottomWidth = 1f;
            header.style.borderBottomColor = new Color(0f, 0f, 0f, 0.2f);

            header.Add(BuildHeaderLabel("Title", TitleColumnWidth));
            header.Add(BuildHeaderLabel("Description", -1f, flexGrow: 1f, marginLeft: 6f));
            header.Add(BuildHeaderLabel("Local", StatusColumnWidth));
            header.Add(BuildHeaderLabel("Remote", RemoteColumnWidth));
            header.Add(BuildHeaderLabel("Card Id", IdColumnWidth));
            header.Add(BuildHeaderLabel("Dirty", DirtyColumnWidth));

            return header;
        }

        private static Label BuildHeaderLabel(string text, float width, float flexGrow = 0f, float marginLeft = 0f)
        {
            var label = new Label(text);
            label.style.unityFontStyleAndWeight = FontStyle.Bold;
            label.style.fontSize = 11;
            label.style.unityTextAlign = TextAnchor.MiddleLeft;
            if (marginLeft > 0f)
                label.style.marginLeft = marginLeft;

            if (flexGrow > 0f)
            {
                label.style.flexGrow = flexGrow;
            }
            else if (width > 0f)
            {
                label.style.width = width;
            }

            return label;
        }

        private static string Preview(string text, int maxChars)
        {
            if (string.IsNullOrWhiteSpace(text))
                return "-";

            var normalized = CollapseWhitespace(text);
            if (normalized.Length <= maxChars)
                return normalized;

            if (maxChars <= 3)
                return normalized.Substring(0, Math.Max(0, maxChars));

            return normalized.Substring(0, maxChars - 3) + "...";
        }

        private static string CollapseWhitespace(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            var sb = new System.Text.StringBuilder(value.Length);
            var lastWasWhitespace = false;

            for (var i = 0; i < value.Length; i++)
            {
                var c = value[i];
                if (char.IsWhiteSpace(c))
                {
                    if (!lastWasWhitespace)
                    {
                        sb.Append(' ');
                        lastWasWhitespace = true;
                    }

                    continue;
                }

                sb.Append(c);
                lastWasWhitespace = false;
            }

            return sb.ToString().Trim();
        }

        private int ComputeDepth(BacklogItemRecord item)
        {
            if (item == null)
                return 0;

            var depth = 0;
            var parentKey = item.parentExternalKey;
            for (var safety = 0; safety < 16; safety++)
            {
                if (string.IsNullOrWhiteSpace(parentKey))
                    break;

                if (!cacheIndexByKey.TryGetValue(parentKey.Trim(), out var parent) || parent == null)
                    break;

                depth++;
                parentKey = parent.parentExternalKey;
            }

            return depth;
        }
    }
}
