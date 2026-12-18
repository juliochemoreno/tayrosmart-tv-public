using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Timer = Tizen.NUI.Timer;

// Live TV only: compiled when the local TV module is present (TVS_LOCAL).
#if TVS_LOCAL
// The programme schedule of every channel, after Vetro's tuner: IServiceGuide.GetProgramList (function code 1), a call Samsung's
// managed client does not expose, built from its own marshalling classes. Unlike GetPresentProgram it answers for any channel,
// also on another frequency than the one tuned (measured on this TV on 2026-12-17: 25-90 ms a channel). Read-only.
public partial class TayroSmartTV
{
    const int ScheduleHours = 8;
    Dictionary<ulong, List<GuideEvent>> tvSchedule = new Dictionary<ulong, List<GuideEvent>>();
    int scheduleReadAt = -100000000;
    bool scheduleBusy;

    static (Dictionary<ulong, List<GuideEvent>> found, string err) ReadSchedules(List<ulong> ids, long start, long seconds)
    {
        var found = new Dictionary<ulong, List<GuideEvent>>();
        object conn = null; Type connT = null;
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Tizen.TV.Broadcast.TVService") ?? Assembly.Load("Tizen.TV.Broadcast.TVService");
            const string ns = "Tizen.TV.Broadcast.TVService.";
            connT = asm.GetTypes().First(t => t.Name == "TVServiceAPIConnection");
            conn = Activator.CreateInstance(connT, any, null, new object[] { "com.samsung.TVService.SignalIFace", "/com/samsung/TVService/SignalObject", true }, null);
            connT.GetMethod("WaitForCreateInterface", any).Invoke(conn, new object[] { "com.samsung.IServiceGuide" });
            Type helperT = asm.GetType(ns + "Core.MarshalHelperProxy", true), fmtT = asm.GetType(ns + "Core.Formatter", true), bufT = asm.GetType(ns + "Core.MessageBuffer", true);
            Type tagT = asm.GetTypes().First(t => t.Name == "TagAttribute");
            var pushIn = helperT.GetMethod("PushIn", new[] { typeof(object) });
            var read = bufT.GetMethod("ReadConcatenated");
            var readP = read.GetParameters();
            foreach (ulong id in ids)
            {
                object helper = Activator.CreateInstance(helperT, true);
                pushIn.Invoke(helper, new object[] { id });
                pushIn.Invoke(helper, new object[] { (uint)start });
                pushIn.Invoke(helper, new object[] { (uint)seconds });
                object fmt = Activator.CreateInstance(fmtT, true), inBuf = Activator.CreateInstance(bufT), outBuf = Activator.CreateInstance(bufT);
                try
                {
                    fmtT.GetMethod("Serialize", hidden).Invoke(fmt, new object[] { Activator.CreateInstance(tagT, any, null, new object[] { (short)1 }, null), helperT.GetField("inList").GetValue(helper) });
                    byte[] request = (byte[])fmtT.GetMethod("GetInputStream", hidden).Invoke(fmt, null);
                    bufT.GetMethod("PushConcatenated").Invoke(inBuf, new object[] { request });
                    if (!(bool)connT.GetMethod("Call").Invoke(conn, new object[] { "com.samsung.IServiceGuide", (short)1, inBuf, outBuf })) continue;
                    int size = Convert.ToInt32(bufT.GetMethod("GetFullBufferSize").Invoke(outBuf, null));
                    if (size <= 0 || size > 1 << 20) continue;
                    var reply = new byte[size];
                    // (byte[], int, int) in older clients, (byte[], uint, uint) from Tizen 9 on.
                    object[] args = { reply, size, 0 };
                    for (int i = 1; i < args.Length && i < readP.Length; i++) args[i] = Convert.ChangeType(args[i], readP[i].ParameterType);
                    read.Invoke(outBuf, args);
                    if (GuideReply.Parse(reply, out var events) && events.Count > 0) found[id] = events;
                }
                finally { (inBuf as IDisposable)?.Dispose(); (outBuf as IDisposable)?.Dispose(); (fmt as IDisposable)?.Dispose(); }
            }
            return (found, null);
        }
        catch (Exception e)
        {
            var x = e is TargetInvocationException t && t.InnerException != null ? t.InnerException : e;
            return (found, x.GetType().Name + ": " + x.Message);
        }
        finally { try { if (conn != null) connT.GetMethod("Destroy", any).Invoke(conn, null); } catch { } }
    }

    // Puts what the stored schedule says is on air into the channels, and reads the schedule again when it is old or no longer
    // covers the present. Cheap to call often.
    void RefreshSchedule()
    {
        ApplySchedule();
        if (scheduleBusy || tvChannels.Count == 0) return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        bool covered = tvSchedule.Count > 0 && tvSchedule.Values.All(v => LauncherLogic.NowNext(v, now).now != null);
        int age = Environment.TickCount - scheduleReadAt;
        if (age < 60000 || (covered && age < 30 * 60000)) return;
        scheduleBusy = true; scheduleReadAt = Environment.TickCount;
        var ids = tvChannels.Select(c => c.Id).ToList();
        int t0 = Environment.TickCount;
        var job = Task.Run(() => { lock (tvsLock) return ReadSchedules(ids, now, ScheduleHours * 3600); });
        var poll = Keep(new Timer(200));
        poll.Tick += (o, e) =>
        {
            if (!job.IsCompleted) return true;
            Drop(poll); scheduleBusy = false;
            if (job.IsFaulted) { Log("schedule-ex", new { (job.Exception?.GetBaseException()).Message }); return false; }
            var (found, err) = job.Result;
            Log("schedule", new { asked = ids.Count, found = found.Count, events = found.Values.Sum(v => v.Count), ms = Environment.TickCount - t0, err });
            if (found.Count > 0) { tvSchedule = found; ApplySchedule(); if (tvFull && FullBannerShown() && browseId == 0 && !padOpen) ShowFullBanner(); }
            return false;
        };
        poll.Start();
    }

    void ApplySchedule()
    {
        var store = tvSchedule;
        if (store.Count == 0) return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var c in tvChannels)
        {
            if (!store.TryGetValue(c.Id, out var events)) continue;
            var cur = LauncherLogic.NowNext(events, now).now;
            if (cur == null || cur.Title.Length == 0) continue;
            c.Program = cur.Title;
            c.Start = DateTimeOffset.FromUnixTimeSeconds(cur.Start).LocalDateTime;
            c.End = DateTimeOffset.FromUnixTimeSeconds(cur.End).LocalDateTime;
        }
    }

    // What follows the programme on air on a channel; null when the schedule does not say.
    GuideEvent NextProgramme(ulong id)
    {
        if (!tvSchedule.TryGetValue(id, out var events)) return null;
        var next = LauncherLogic.NowNext(events, DateTimeOffset.UtcNow.ToUnixTimeSeconds()).next;
        return next != null && next.Title.Length > 0 ? next : null;
    }
}
#endif
