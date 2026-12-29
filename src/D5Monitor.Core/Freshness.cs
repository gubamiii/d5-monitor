namespace D5Monitor.Core;

public static class Freshness
{
    // A slow share, suspended PC or a blocked UI queue can outlive an individual peer's
    // heartbeat. Expire the original observations, not the time the window received them.
    public static Frame Refresh(Frame frame, Loaded loaded, DateTimeOffset now, out DateTimeOffset nextCheck)
    {
        var p = loaded.Profile;
        var timeout = TimeSpan.FromSeconds(p.TimeoutSeconds);
        var drift = TimeSpan.FromSeconds(5);
        bool stalled = now - frame.Timestamp >= timeout || frame.Timestamp - now > drift;
        nextCheck = stalled ? DateTimeOffset.MaxValue : frame.Timestamp + timeout;
        List<NodeView>? adjusted = null;
        var nodes = frame.Board.Nodes;
        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            if (!node.Fresh || node.Last == null) continue;
            var update = node.Last.Updated;
            var seen = node.Seen ?? frame.Timestamp;
            var oldest = update < seen ? update : seen;
            if (stalled || now - oldest >= timeout || update - now > drift || seen - now > drift)
            {
                adjusted ??= [.. nodes];
                adjusted[i] = node with { Fresh = false, Problem = "Сохранённый снимок" };
            }
            else if (oldest + timeout < nextCheck) nextCheck = oldest + timeout;
        }
        if (adjusted == null && !stalled) return frame;
        var board = StatusEngine.Calculate(p, frame.Team?.Catalog ?? loaded.Catalog, adjusted ?? nodes, now,
            (!p.Shared || !stalled) && frame.Team?.Healthy != false, frame.SeenMailKeys);
        return stalled ? frame with
        {
            Board = board, Error = "Обновление задерживается. Показан устаревший снимок.",
            Inspection = frame.Inspection with { Failed = true, SignedOut = false }, Unbound = []
        } : frame with { Board = board };
    }
}
