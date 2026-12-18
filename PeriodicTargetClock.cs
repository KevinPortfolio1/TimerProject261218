using System;

public enum EventPhase
{
    Waiting,
    Warning,
    Active
}

public sealed record EventScheduleState(
    EventPhase Phase,
    DateTimeOffset CurrentWindowStart,
    DateTimeOffset NextTargetTime,
    TimeSpan RemainingToTarget,
    TimeSpan RemainingInCurrentPhase,
    string LocationHint);

public sealed class PeriodicTargetClock
{
    private static readonly TimeSpan ActiveDuration = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan CooldownAfterEnd = TimeSpan.FromHours(36);
    private static readonly TimeSpan WarningLeadTime = TimeSpan.FromHours(1);
    private static readonly TimeSpan FullCycle = ActiveDuration + CooldownAfterEnd; // 36h 15m

    private readonly DateTimeOffset _anchorStartTime;
    private readonly string _locationHint;

    public PeriodicTargetClock(DateTimeOffset anchorStartTime, string locationHint)
    {
        _anchorStartTime = anchorStartTime;
        _locationHint = locationHint;
    }

    public EventScheduleState Evaluate(DateTimeOffset now)
    {
        long elapsedTicks = (now - _anchorStartTime).Ticks;
        long cycleTicks = FullCycle.Ticks;
        long cycleIndex = (long)Math.Floor((double)elapsedTicks / cycleTicks);

        long offsetTicks = checked(cycleIndex * cycleTicks);
        DateTimeOffset cycleStart = _anchorStartTime + TimeSpan.FromTicks(offsetTicks);
        DateTimeOffset activeEnd = cycleStart + ActiveDuration;
        DateTimeOffset warningStart = cycleStart - WarningLeadTime;

        // 1. 目前正在開啟中（15 分鐘內）
        if (now >= cycleStart && now < activeEnd)
        {
            DateTimeOffset nextTarget = cycleStart + FullCycle;
            return new EventScheduleState(
                EventPhase.Active,
                cycleStart,
                nextTarget,
                nextTarget - now,
                activeEnd - now,
                $"【進行中】{_locationHint}");
        }

        // 2. 進入出現前 1 小時預告區間
        if (now >= warningStart && now < cycleStart)
        {
            return new EventScheduleState(
                EventPhase.Warning,
                warningStart,
                cycleStart,
                cycleStart - now, // 目標時間 - 目前時間
                cycleStart - now,
                $"【預告提示】即將出現在 {_locationHint}");
        }

        // 3. 等待開啟：若 now 早於本輪 warningStart，目標就是本輪 cycleStart；否則就是下一輪 cycleStart + FullCycle
        DateTimeOffset nextTargetStart = now < warningStart
            ? cycleStart
            : cycleStart + FullCycle;

        TimeSpan diffToTarget = nextTargetStart - now; // 目標時間 - 目前時間

        return new EventScheduleState(
            EventPhase.Waiting,
            activeEnd,
            nextTargetStart,
            diffToTarget,
            diffToTarget,
            $"目標地點：{_locationHint}");
    }
}