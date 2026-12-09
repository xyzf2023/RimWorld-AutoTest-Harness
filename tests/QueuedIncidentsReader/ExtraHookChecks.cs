using System.Text.Json;
using RimWorld;
using Verse;

internal static partial class IncidentFixture
{
    private static void ExtraHookChecks(Func<string, string, int, JsonElement> read,
        Func<string, string, string, int, JsonElement> sample)
    {
        const string def = "Flashstorm";
        const int scheduledTick = 400;
        var map = Setup(scheduledTick);
        var queue = Find.Storyteller.incidentQueue;
        var target = map.GetUniqueLoadID();
        JsonElement Execution(JsonElement snapshot) => snapshot.GetProperty("execution");
        JsonElement[] Rows(JsonElement snapshot) => Execution(snapshot).GetProperty("events").EnumerateArray().ToArray();
        var retry = Add(map, def, scheduledTick, 4000, false);
        read(target, def, 128);
        queue.IncidentQueueTick();
        var first = read(target, def, 128);
        long firstId = Rows(first).Single(e => e.GetProperty("outcome").GetString() == "retainedForRetry")
            .GetProperty("instanceId").GetInt64();
        // 在原版种子确定的重试时刻前后各走一轮，核对确实执行了第二次调用。
        int interval = QueuedIncident.RetryIntervalTicks;
        int phase = Rand.RangeSeeded(0, interval, scheduledTick);
        int next = scheduledTick + 2;
        next += (phase - next % interval + interval) % interval;
        Clock(next - 1);
        int previousCalls = fireCalls;
        queue.IncidentQueueTick();
        Program.Check("retry off its seeded tick makes no call", fireCalls == previousCalls);
        Clock(next);
        queue.IncidentQueueTick();
        var repeated = sample("retryRejectedAgain", target, def, 128);
        var second = Rows(repeated).Where(e => e.GetProperty("wasRetry").GetBoolean()).ToArray();
        Program.Check("second rejection remains queued for the same instance", fireCalls == previousCalls + 1 &&
            queue.Count == 1 && retry.TriedToFire && second.All(e => e.GetProperty("instanceId").GetInt64() == firstId &&
                e.GetProperty("ticksGame").GetInt32() == next) &&
            second.Select(e => e.GetProperty("outcome").GetString()).SequenceEqual(["attempted","rejected","retainedForRetry"]));

        // 在独立游戏对象中让受控 TryFire 抛出异常，中断原版 Notify 和 Remove。
        map = Setup(scheduledTick);
        queue = Find.Storyteller.incidentQueue;
        var throwing = Add(map, def, scheduledTick, 0, false);
        Responses.Remove(throwing.FiringIncident);
        var before = read(target, def, 128);
        try
        {
            queue.IncidentQueueTick();
            throw new InvalidOperationException("Expected the fixture TryFire exception to propagate.");
        }
        catch (KeyNotFoundException) { }
        var interrupted = sample("tryFireException", target, def, 128);
        Program.Check("attempt exception propagates, no removal, no fabricated terminal outcome",
            queue.Count == 1 && !throwing.TriedToFire &&
            Rows(interrupted).All(e => e.GetProperty("outcome").GetString() == "attempted"));
        var interruptedWindow = Execution(interrupted);
        Program.Check("exception marks the observed interval insufficient",
            !interruptedWindow.GetProperty("available").GetBoolean() ||
            interruptedWindow.GetProperty("epoch").GetString() != Execution(before).GetProperty("epoch").GetString() ||
            interruptedWindow.GetProperty("discardedThrough").GetInt64() > Execution(before).GetProperty("through").GetInt64());
        Responses.Add(throwing.FiringIncident, true);
        queue.IncidentQueueTick();
        var recovered = sample("afterTryFireException", target, def, 128);
        Program.Check("new invocation after exception can prove consumption inside a fresh interval", queue.Count == 0 &&
            Rows(recovered).Count(e => e.GetProperty("outcome").GetString() == "successfullyConsumed" &&
                e.GetProperty("sequence").GetInt64() > interruptedWindow.GetProperty("through").GetInt64()) == 1);

        // 原版空重试成功消费产生两行。第 129 次调用使最早的两行被环形记录淘汰。
        map = Setup(scheduledTick);
        queue = Find.Storyteller.incidentQueue;
        read(target, def, 128);
        for (int i = 0; i < 128; i++) Add(map, def, scheduledTick, 0, true);
        queue.IncidentQueueTick();
        var full = Execution(read(target, def, 128));
        Add(map, def, scheduledTick, 0, true);
        queue.IncidentQueueTick();
        var overflow = Execution(read(target, def, 128));
        var retained = overflow.GetProperty("events");
        Program.Check("256-event boundary retains every row, the next call drops exactly the oldest two",
            full.GetProperty("through").GetInt64() == 256 && full.GetProperty("discardedThrough").GetInt64() == 0 &&
            retained.GetArrayLength() == 256 && overflow.GetProperty("discardedThrough").GetInt64() == 2 &&
            overflow.GetProperty("through").GetInt64() == 258 && retained[0].GetProperty("sequence").GetInt64() == 3 &&
            retained[255].GetProperty("sequence").GetInt64() == 258);
    }
}
