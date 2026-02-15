using UnityEditor;

namespace CodecksBacklog.Editor.Adapters
{
    public sealed class EditorPrefsTokenStore
    {
        public string LoadToken(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return string.Empty;

            return EditorPrefs.GetString(key, string.Empty);
        }

        public void SaveToken(string key, string token)
        {
            if (string.IsNullOrWhiteSpace(key))
                return;

            EditorPrefs.SetString(key, token ?? string.Empty);
        }
    }
}
