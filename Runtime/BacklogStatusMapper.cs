using System;

namespace CodecksBacklog.Core
{
    public static class BacklogStatusMapper
    {
        public static BacklogStatus FromText(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return BacklogStatus.Unknown;

            var normalized = value.Trim().ToLowerInvariant();
            if (normalized.Contains("not started") || normalized.Contains("todo") || normalized.Contains("to do") || normalized.Contains("backlog"))
                return BacklogStatus.NotStarted;
            if (normalized.Contains("in progress") || normalized.Contains("progress") || normalized.Contains("started"))
                return BacklogStatus.InProgress;
            if (normalized.Contains("standby") || normalized.Contains("blocked") || normalized.Contains("on hold") || normalized.Contains("snooz"))
                return BacklogStatus.Standby;
            if (normalized.Contains("done") || normalized.Contains("complete") || normalized.Contains("closed"))
                return BacklogStatus.Done;

            return BacklogStatus.Unknown;
        }

        public static string ToCodecksStatus(BacklogStatus status)
        {
            switch (status)
            {
                case BacklogStatus.Done:
                    return "done";
                case BacklogStatus.InProgress:
                    return "started";
                case BacklogStatus.Standby:
                    return "started";
                case BacklogStatus.NotStarted:
                    return "not_started";
                default:
                    return "not_started";
            }
        }

        public static BacklogStatus FromCodecksStatus(string status)
        {
            if (string.IsNullOrWhiteSpace(status))
                return BacklogStatus.Unknown;

            if (string.Equals(status, "done", StringComparison.OrdinalIgnoreCase))
                return BacklogStatus.Done;
            if (string.Equals(status, "started", StringComparison.OrdinalIgnoreCase))
                return BacklogStatus.InProgress;
            if (string.Equals(status, "not_started", StringComparison.OrdinalIgnoreCase))
                return BacklogStatus.NotStarted;

            return BacklogStatus.Unknown;
        }
    }
}
