using System;
using System.Collections.Generic;
using CodecksBacklog.Core;
using UnityEngine;
#if ODIN_INSPECTOR
using Sirenix.OdinInspector;
#endif

namespace CodecksBacklog.Editor.Cache
{
    public sealed class CodecksBacklogCacheSO : ScriptableObject
    {
#if ODIN_INSPECTOR
        [TableList(AlwaysExpanded = true, ShowIndexLabels = true)]
#endif
        public List<BacklogItemRecord> items = new List<BacklogItemRecord>();
        public string lastImportUtc = string.Empty;
        public string lastPullUtc = string.Empty;
        public string lastPushUtc = string.Empty;
        public string lastWriteUtc = string.Empty;
        public string lastError = string.Empty;

        public void TouchImport()
        {
            lastImportUtc = DateTime.UtcNow.ToString("O");
        }

        public void TouchPull()
        {
            lastPullUtc = DateTime.UtcNow.ToString("O");
        }

        public void TouchPush()
        {
            lastPushUtc = DateTime.UtcNow.ToString("O");
        }

        public void TouchWrite()
        {
            lastWriteUtc = DateTime.UtcNow.ToString("O");
        }
    }
}
