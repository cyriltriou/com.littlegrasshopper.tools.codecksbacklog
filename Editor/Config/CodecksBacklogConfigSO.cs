using UnityEngine;

namespace CodecksBacklog.Editor.Config
{
    [CreateAssetMenu(
        fileName = "CodecksBacklogConfig",
        menuName = "Roguelite Survivor/Tools/Codecks Backlog Config",
        order = 1000)]
    public sealed class CodecksBacklogConfigSO : ScriptableObject
    {
        [Header("Codecks Account")]
        public string accountSlug = string.Empty;
        public string queryEndpoint = "https://api.codecks.io/";
        public string dispatchEndpoint = "https://api.codecks.io/dispatch";

        [Header("Project Scope (Pull/Push)")]
        [Tooltip("Optional project scope for Pull/Push. If set, only decks belonging to this project are included. Accepts project name or publicPath (and usually works with the project id as well). Leave empty to include all decks in the account.")]
        public string projectScope = string.Empty;

        [Header("Deck Scope (Pull/Push)")]
        [TextArea(2, 6)]
        [Tooltip("Optional deck scope for Pull/Push. One deck per line (title, spaceId, or slug). If Project Scope is set, this list is evaluated within that project. Leave empty to include all decks (in the selected project scope).")]
        public string deckScope = string.Empty;

        [Header("Default Deck (Create)")]
        public string targetDeckId = string.Empty;
        public string targetDeckSlug = string.Empty;

        [Header("Pull Options")]
        [Tooltip("When enabled, Pull will include cards even if they don't contain the '<!-- codecks-backlog-key:... -->' marker. A fallback key will be generated from the card id so the cards can be listed locally.")]
        public bool includeCardsWithoutBacklogKey = false;

        [Header("Automation")]
        [Tooltip("When enabled, status changes imported from Backlog.md or edited in the list schedule an automatic Push.")]
        public bool autoPushStatusOnChange = false;
        [Tooltip("When enabled, Import Backlog and local edits can trigger a full automatic Push (create + update), not only linked status changes.")]
        public bool autoPushFullSyncOnChange = false;
        [Tooltip("Safety guard for full auto-sync: if a push would create more than this number of new cards, auto-sync is skipped. Manual Push is unaffected.")]
        public int autoPushMaxCreatePerRun = 50;
        [Tooltip("Delay (milliseconds) before auto-push starts, to coalesce rapid status edits.")]
        public int autoPushDebounceMs = 1200;

        [Header("Local Source")]
        public string actionPlanPath = "Assets/Game/Docs/Backlog.md";

        [Header("Storage")]
        public string cacheAssetPath = "Assets/BacklogTools/CodecksBacklog/Cache/CodecksBacklogCache.asset";
        public string tokenEditorPrefsKey = "CodecksBacklog.ApiToken";
    }
}
