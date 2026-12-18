namespace XFlow.Crm.Core.Projects;

/// <summary>A scheduled bar. A milestone is an instant (zero duration) on its <see cref="Start"/> date.</summary>
public sealed record ScheduleTask(long Id, DateOnly Start, DateOnly End, bool IsMilestone = false);
public sealed record ScheduleLink(long PredecessorId, long SuccessorId, string Type = "FS", int LagDays = 0);
public sealed record CriticalPathResult(IReadOnlySet<long> CriticalTaskIds, IReadOnlyDictionary<long, int> TotalFloatDays, DateOnly ProjectEnd);

/// <summary>
/// Critical path (CPM) over the planned dates, measured in WORKING days of the given calendar (default Mon–Fri), so a
/// Friday→Monday hand-over is not mistaken for 2 days of float. Durations are the working days of each bar; the forward pass
/// respects FS/SS/FF/SF links with lag, the backward pass from the project end gives total float. Tasks with zero float
/// are critical. Milestones have zero duration: they take no working day, a successor can start on the milestone's day, and a
/// milestone that ends the project makes its own date the project end. Throws on dependency cycles.
/// </summary>
public static class CriticalPath
{
    public static CriticalPathResult Compute(IReadOnlyList<ScheduleTask> tasks, IReadOnlyList<ScheduleLink> links, WorkCalendar? calendar = null)
    {
        var cal = calendar ?? WorkCalendar.Default;
        if (tasks.Count == 0) return new CriticalPathResult(new HashSet<long>(), new Dictionary<long, int>(), DateOnly.MinValue);
        var byId = tasks.ToDictionary(t => t.Id);
        var validLinks = links.Where(l => byId.ContainsKey(l.PredecessorId) && byId.ContainsKey(l.SuccessorId)).ToList();
        var order = TopologicalOrder(tasks.Select(t => t.Id).ToList(), validLinks);
        var origin = tasks.Min(t => t.Start);
        var last = tasks.Max(t => t.End > t.Start ? t.End : t.Start);
        // working-day index of every date in range: index(d) = number of working days in [origin, d)
        var span = last.DayNumber - origin.DayNumber + 2;
        var index = new int[span];
        var workDates = new List<DateOnly>();
        for (var i = 0; i < span; i++)
        {
            index[i] = workDates.Count;
            var d = DateOnly.FromDayNumber(origin.DayNumber + i);
            if (cal.IsWorkingDay(d)) workDates.Add(d);
        }
        int Day(DateOnly d) => index[d.DayNumber - origin.DayNumber];
        var dur = tasks.ToDictionary(t => t.Id, t => t.IsMilestone ? 0 : Math.Max(1, Day(t.End) + (cal.IsWorkingDay(t.End) ? 1 : 0) - Day(t.Start)));

        // forward pass: ES/EF (EF exclusive)
        var es = new Dictionary<long, int>(); var ef = new Dictionary<long, int>();
        foreach (var id in order)
        {
            var start = Day(byId[id].Start);
            foreach (var l in validLinks.Where(l => l.SuccessorId == id))
            {
                var p = l.PredecessorId;
                var req = l.Type switch
                {
                    "SS" => es[p] + l.LagDays,
                    "FF" => ef[p] + l.LagDays - dur[id],
                    "SF" => es[p] + l.LagDays - dur[id],
                    _ => ef[p] + l.LagDays
                };
                start = Math.Max(start, req);
            }
            es[id] = start; ef[id] = start + dur[id];
        }
        var projectEnd = ef.Values.Max();

        // backward pass: LS/LF
        var lf = new Dictionary<long, int>(); var ls = new Dictionary<long, int>();
        foreach (var id in Enumerable.Reverse(order))
        {
            var finish = projectEnd;
            foreach (var l in validLinks.Where(l => l.PredecessorId == id))
            {
                var s = l.SuccessorId;
                var req = l.Type switch
                {
                    "SS" => ls[s] - l.LagDays + dur[id],
                    "FF" => lf[s] - l.LagDays,
                    "SF" => lf[s] - l.LagDays + dur[id],   // SF: finish(s) >= start(p) + lag
                    _ => ls[s] - l.LagDays
                };
                finish = Math.Min(finish, req);
            }
            lf[id] = finish; ls[id] = finish - dur[id];
        }
        var floats = order.ToDictionary(id => id, id => ls[id] - es[id]);
        var critical = floats.Where(kv => kv.Value <= 0).Select(kv => kv.Key).ToHashSet();
        // date at a working-day index (indexes past the planned range continue on the calendar)
        DateOnly DateAt(int i)
        {
            if (i < workDates.Count) return workDates[i];
            var d = workDates.Count > 0 ? workDates[^1] : origin.AddDays(-1);
            for (var k = workDates.Count; k <= i; k++) d = cal.NextWorkingDay(d.AddDays(1));
            return d;
        }
        // project end = the latest finishing task: a regular task ends on its last working day (EF is exclusive); a milestone is
        // an instant on its own date (or on the working day it was pushed to by its predecessors)
        var endDate = order.Where(id => ef[id] == projectEnd)
            .Select(id => byId[id].IsMilestone
                ? (es[id] == Day(byId[id].Start) ? byId[id].Start : DateAt(es[id]))
                : DateAt(ef[id] - 1))
            .Max();
        return new CriticalPathResult(critical, floats, endDate);
    }

    public static IReadOnlyList<long> TopologicalOrder(IReadOnlyList<long> ids, IReadOnlyList<ScheduleLink> links)
    {
        var indeg = ids.ToDictionary(i => i, _ => 0);
        foreach (var l in links) if (indeg.ContainsKey(l.SuccessorId) && indeg.ContainsKey(l.PredecessorId)) indeg[l.SuccessorId]++;
        var queue = new Queue<long>(ids.Where(i => indeg[i] == 0));
        var result = new List<long>();
        while (queue.Count > 0)
        {
            var n = queue.Dequeue(); result.Add(n);
            foreach (var l in links.Where(l => l.PredecessorId == n && indeg.ContainsKey(l.SuccessorId)))
                if (--indeg[l.SuccessorId] == 0) queue.Enqueue(l.SuccessorId);
        }
        if (result.Count != ids.Count) throw new InvalidOperationException("Task dependencies contain a cycle");
        return result;
    }

    /// <summary>True when adding pred→succ would create a cycle.</summary>
    public static bool WouldCreateCycle(IReadOnlyList<ScheduleLink> existing, long predecessorId, long successorId)
    {
        if (predecessorId == successorId) return true;
        var stack = new Stack<long>(new[] { successorId });
        var seen = new HashSet<long>();
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (n == predecessorId) return true;
            if (!seen.Add(n)) continue;
            foreach (var l in existing.Where(l => l.PredecessorId == n)) stack.Push(l.SuccessorId);
        }
        return false;
    }
}
